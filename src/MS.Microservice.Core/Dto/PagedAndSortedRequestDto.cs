namespace MS.Microservice.Core.Dto
{
    public class PagedAndSortedRequestDto : PagedRequestDto
    {
        public string? Sorting
        {
            get; set;
        }
    }
}
